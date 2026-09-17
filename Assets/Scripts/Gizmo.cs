using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
public class CheckCenterOfMass : MonoBehaviour
{
    private Rigidbody rb;

    void OnDrawGizmos()
    {
        if (rb == null) rb = GetComponent<Rigidbody>();
        
        // 월드 좌표 기준의 무게 중심 계산
        Vector3 worldCOM = transform.TransformPoint(rb.centerOfMass);

        // 씬 뷰에 빨간색 구체로 무게 중심 표시
        Gizmos.color = Color.red;
        Gizmos.DrawSphere(worldCOM, 0.1f);
    }
}