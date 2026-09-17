using UnityEngine;

public class FinishZone : MonoBehaviour
{
    [Header("Training Manager")]
    public TrainingManager trainingManager;

    [Header("이 FinishZone의 구간 번호")]
    public int sectionIndex = 0;

    private void OnTriggerEnter(Collider other)
    {
        if (trainingManager == null)
            return;

        Rigidbody rb =
            other.GetComponentInParent<Rigidbody>();

        // 지나간 물체가 학습 차량인지 확인
        if (rb == null || rb != trainingManager.car)
            return;

        // 현재 학습 중인 구간의 FinishZone인지 확인
        if (sectionIndex != trainingManager.currentSection)
            return;

        Debug.Log(
            "Section " +
            sectionIndex +
            " Finish 도착!"
        );

        // 다음 구간으로 가지 않고
        // 현재 구간 StartZone으로 다시 복귀
        trainingManager.ResetCurrentSection();
    }
}